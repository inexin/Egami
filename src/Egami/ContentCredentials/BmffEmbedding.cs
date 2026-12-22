using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>
/// A manifest store in an ISO base media file, such as a HEIF, HEIC or AVIF image (C2PA A.5): a top-level <c>uuid</c> box after
/// <c>ftyp</c>, and a BMFF hash (16.3.2) that leaves it out. Everything after the box moves, so the offsets that point after it are
/// changed to what they will be before the file is hashed: those of <c>iloc</c>, <c>stco</c> and <c>co64</c>. The hash holds each
/// box with its offset in the file (two-pass approach of 16.3.2.2).
/// </summary>
internal sealed class BmffEmbedding : StoreEmbedding
{
    private const int StoreBoxOverhead = 8 + 16 + 4 + 9 + 8; // header, user type, version and flags, "manifest\0", first Merkle offset
    private const int MaxOffsets = 4_000_000;

    private readonly List<BmffBox> _roots;
    private readonly List<BmffBox> _removed;
    private readonly long _insertAt;
    private readonly List<OffsetField> _fields;

    private BmffEmbedding(long length, List<BmffBox> roots, List<BmffBox> removed, long insertAt, List<OffsetField> fields)
        : base(length)
    {
        _roots = roots;
        _removed = removed;
        _insertAt = insertAt;
        _fields = fields;
    }

    internal override bool IsBmff => true;

    internal override bool HashDependsOnStoreLength => true;

    internal override long WrappedLength(int storeLength) => StoreBoxOverhead + (long)storeLength;

    internal override IReadOnlyList<Part> Parts(int storeLength) => [.. Boxes(storeLength).SelectMany(b => b.Parts)];

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store)
    {
        Span<byte> head = stackalloc byte[StoreBoxOverhead];
        head.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(head, (uint)(StoreBoxOverhead + store.Length));
        "uuid"u8.CopyTo(head[4..]);
        SigningUserType.CopyTo(head[8..]);
        "manifest"u8.CopyTo(head[28..]); // after the version and flags, which are zero; its terminating zero and the offset follow
        destination.Write(head);
        destination.Write(store);
    }

    private static ReadOnlySpan<byte> SigningUserType => ManifestSigner.C2paUserType;

    internal override byte[] Hash(Stream source, long start, int storeLength)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81_920);
        Span<byte> offset = stackalloc byte[8];
        try
        {
            foreach ((long at, bool excluded, List<Part> parts) in Boxes(storeLength))
            {
                if (excluded)
                {
                    continue;
                }

                BinaryPrimitives.WriteInt64BigEndian(offset, at);
                hash.AppendData(offset);
                foreach (Part part in parts)
                {
                    Feed(part, source, start, buffer, hash.AppendData);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return hash.GetHashAndReset();
    }

    // The top-level boxes of the signed file, in order, each with where it is, whether the hash leaves it out, and its pieces.
    private List<(long At, bool Excluded, List<Part> Parts)> Boxes(int storeLength)
    {
        long wrapped = WrappedLength(storeLength);
        if (wrapped > uint.MaxValue)
        {
            throw new UnsupportedFormatException("The manifest store is too large for a box with a 4-byte size.");
        }

        Remap map = new([.. _removed.Select(r => (r.Offset, r.Size))], _insertAt, wrapped);
        List<Patch> patches = [];
        foreach (OffsetField field in _fields)
        {
            long value = field.Old + (map[field.Points] - field.Points);
            if (value != field.Old)
            {
                if (value < 0 || (field.Width == 4 && value > uint.MaxValue))
                {
                    throw new UnsupportedFormatException("An offset of the file no longer fits its field once the store is added: use 8-byte offsets (co64) for a file this large.");
                }

                byte[] bytes = new byte[field.Width];
                if (field.Width == 4)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
                }
                else
                {
                    BinaryPrimitives.WriteUInt64BigEndian(bytes, (ulong)value);
                }

                patches.Add(new Patch(field.At, bytes));
            }
        }

        patches.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        List<(long, bool, List<Part>)> boxes = [];
        long position = 0;
        bool inserted = false;
        void Insert()
        {
            if (inserted)
            {
                return;
            }

            inserted = true;
            boxes.Add((position, true, [Part.Wrapped(wrapped)]));
            position += wrapped;
        }

        foreach (BmffBox root in _roots)
        {
            if (root.Offset >= _insertAt)
            {
                Insert();
            }

            if (_removed.Contains(root))
            {
                continue;
            }

            List<Part> parts = [];
            AddRange(parts, root.Offset, root.Size, patches);
            bool excluded = root.Type == "mfra";
            if (excluded)
            {
                parts = [.. parts.Select(p => p with { Excluded = true })];
            }

            boxes.Add((position, excluded, parts));
            position += root.Size;
        }

        Insert();
        return boxes;
    }

    /// <summary>A field of the source that holds an offset in the file, and the position in the file that it names.</summary>
    private readonly record struct OffsetField(long At, int Width, long Old, long Points);

    internal static new BmffEmbedding Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        stream.Position = start;
        AssetReader reader = new(stream, SafetyLimits.Default, length);
        List<BmffBox> roots = BmffBoxes.Read(reader);
        if (roots.Count == 0 || roots[0].Type != "ftyp" || roots[^1].End != length)
        {
            throw new CorruptDataException("BMFF", 0, "The file is not a sequence of boxes that begins with ftyp.");
        }

        Span<byte> head = stackalloc byte[40];
        if (reader.Read(roots[0].Offset, head[..4]) == 4 && BinaryPrimitives.ReadUInt32BigEndian(head) == 0)
        {
            // The store goes after ftyp, which would then be where the file ends, inside the box.
            throw new CorruptDataException("BMFF", roots[0].Offset, "The ftyp box runs to the end of the file.");
        }

        List<BmffBox> removed = [];
        foreach (BmffBox root in roots)
        {
            if (root.Type is "moof" or "sidx")
            {
                throw new UnsupportedFormatException("Content Credentials cannot be written into a fragmented file here: the offsets of its fragments are not changed.");
            }

            if (root.Type == "uuid" && root.Size >= root.Header + 16 + 4 + 1 && reader.Read(root.Offset + root.Header, head) is int read and >= 21
                && head[..16].SequenceEqual(SigningUserType))
            {
                ReadOnlySpan<byte> purpose = head[20..read];
                if (purpose.StartsWith("merkle"u8))
                {
                    throw new UnsupportedFormatException("Content Credentials cannot be written into a file whose hash uses Merkle trees here.");
                }

                removed.Add(root);
            }
        }

        List<OffsetField> fields = [];
        foreach (BmffBox root in roots)
        {
            if (root.Type == "meta")
            {
                foreach (BmffBox child in root.Children.Where(c => c.Type == "iloc"))
                {
                    ReadLocations(reader, child, fields);
                }
            }
            else if (root.Type == "moov")
            {
                foreach (BmffBox table in Descend(root, "trak", "mdia", "minf", "stbl"))
                {
                    if (table.Children.Exists(c => c.Type == "saio"))
                    {
                        throw new UnsupportedFormatException("Content Credentials cannot be written into a file with auxiliary information offsets (saio) here.");
                    }

                    foreach (BmffBox offsets in table.Children.Where(c => c.Type is "stco" or "co64"))
                    {
                        ReadChunks(reader, offsets, fields);
                    }
                }
            }

            if (fields.Count > MaxOffsets)
            {
                throw new UnsupportedFormatException("The file holds more chunk or item offsets than can be kept.");
            }
        }

        long insertAt = roots[0].End;
        return new BmffEmbedding(length, roots, removed, insertAt, fields);
    }

    private static IEnumerable<BmffBox> Descend(BmffBox box, params string[] path)
    {
        IEnumerable<BmffBox> level = [box];
        foreach (string step in path)
        {
            level = level.SelectMany(b => b.Children.Where(c => c.Type == step));
        }

        return level;
    }

    // stco and co64: a full box, an entry count, then one offset per chunk.
    private static void ReadChunks(AssetReader reader, BmffBox box, List<OffsetField> fields)
    {
        int width = box.Type == "co64" ? 8 : 4;
        Span<byte> head = stackalloc byte[8];
        long contentAt = box.Offset + box.Header;
        if (!reader.TryRead(contentAt, head))
        {
            throw new CorruptDataException("BMFF", contentAt, "A chunk offset box is cut off.");
        }

        long count = BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
        if (count > (box.End - contentAt - 8) / width)
        {
            throw new CorruptDataException("BMFF", contentAt, "A chunk offset box lists more entries than it holds.");
        }

        byte[] data = new byte[count * width];
        if (!reader.TryRead(contentAt + 8, data))
        {
            throw new CorruptDataException("BMFF", contentAt, "A chunk offset box is cut off.");
        }

        for (long i = 0; i < count; i++)
        {
            long value = width == 8
                ? (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan((int)(i * 8))), long.MaxValue / 2)
                : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)(i * 4)));
            fields.Add(new OffsetField(contentAt + 8 + (i * width), width, value, value));
        }
    }

    // iloc (ISO/IEC 14496-12, 8.11.3): the items stored in the file by offset, whose extents move with what is before them.
    private static void ReadLocations(AssetReader reader, BmffBox box, List<OffsetField> fields)
    {
        long end = box.End;
        long at = box.Offset + box.Header;
        byte[] data = new byte[end - at];
        if (data.Length > 64 * 1024 * 1024 || !reader.TryRead(at, data))
        {
            throw new CorruptDataException("BMFF", at, "An item location box is too large or cut off.");
        }

        int position = 0;
        bool Have(int count) => position + count <= data.Length;
        if (!Have(8))
        {
            throw new CorruptDataException("BMFF", at, "An item location box is cut off.");
        }

        int version = data[0];
        int offsetSize = data[4] >> 4;
        int lengthSize = data[4] & 15;
        int baseSize = data[5] >> 4;
        int indexSize = version is 1 or 2 ? data[5] & 15 : 0;
        position = 6;
        long items;
        if (version < 2)
        {
            items = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            position += 2;
        }
        else
        {
            if (!Have(4))
            {
                throw new CorruptDataException("BMFF", at, "An item location box is cut off.");
            }

            items = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            position += 4;
        }

        if (version > 2 || offsetSize is not (0 or 4 or 8) || baseSize is not (0 or 4 or 8) || lengthSize is not (0 or 4 or 8) || indexSize is not (0 or 4 or 8))
        {
            throw new UnsupportedFormatException("The item location box has a version or field sizes this does not read.");
        }

        ulong Number(int index, int size) => size == 8 ? BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(index)) : size == 4 ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(index)) : 0;

        for (long item = 0; item < items; item++)
        {
            int idSize = version < 2 ? 2 : 4;
            if (!Have(idSize + (version >= 1 ? 2 : 0) + 2 + baseSize + 2))
            {
                throw new CorruptDataException("BMFF", at + position, "An item location box is cut off.");
            }

            position += idSize;
            int method = 0;
            if (version >= 1)
            {
                method = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position)) & 15;
                position += 2;
            }

            int reference = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            position += 2;
            int baseAt = position;
            long baseOffset = (long)Math.Min(Number(position, baseSize), long.MaxValue / 4);
            position += baseSize;
            int extents = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            position += 2;
            List<(int At, long Offset)> offsets = [];
            for (int e = 0; e < extents; e++)
            {
                if (!Have(indexSize + offsetSize + lengthSize))
                {
                    throw new CorruptDataException("BMFF", at + position, "An item location box is cut off.");
                }

                position += indexSize;
                offsets.Add((position, (long)Math.Min(Number(position, offsetSize), long.MaxValue / 4)));
                position += offsetSize + lengthSize;
            }

            // Only items in this file, by file offset, point at bytes that move.
            if (method != 0 || reference != 0 || offsets.Count == 0)
            {
                continue;
            }

            if (baseSize > 0)
            {
                // The base carries the item, and every extent is relative to it.
                fields.Add(new OffsetField(at + baseAt, baseSize, baseOffset, baseOffset + offsets[0].Offset));
            }
            else if (offsetSize > 0)
            {
                foreach ((int fieldAt, long offset) in offsets)
                {
                    fields.Add(new OffsetField(at + fieldAt, offsetSize, offset, offset));
                }
            }
        }
    }
}
