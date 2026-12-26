using System.Buffers.Binary;

namespace Egami.ContentCredentials;

/// <summary>
/// A manifest store in a JPEG XL file (C2PA A.3.11): a top-level <c>jumb</c> box of its own, which is the store. A bare codestream
/// has no boxes, so it is put in a container first: the signature box, <c>ftyp</c>, the store and a <c>jxlc</c> box.
/// </summary>
internal sealed class JxlEmbedding : StoreEmbedding
{
    private static readonly byte[] Signature = [0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A];
    private static readonly byte[] FileType = [0, 0, 0, 20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'j', (byte)'x', (byte)'l', (byte)' ', 0, 0, 0, 0, (byte)'j', (byte)'x', (byte)'l', (byte)' '];

    private readonly bool _bare;
    private readonly List<(long Offset, long Length)> _kept;
    private readonly long _insertAt;

    private JxlEmbedding(long length, bool bare, List<(long Offset, long Length)> removed, long insertAt)
        : base(length)
    {
        _bare = bare;
        _kept = Kept(length, removed);
        _insertAt = insertAt;
    }

    internal override long WrappedLength(int storeLength) => storeLength;

    internal override IReadOnlyList<Part> Parts(int storeLength)
    {
        if (!_bare)
        {
            return Splice(_kept, _insertAt, parts => parts.Add(Part.Wrapped(storeLength)));
        }

        // A box's length is 4 bytes; a larger codestream would need the extended length.
        byte[] header = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(SourceLength + 8));
        "jxlc"u8.CopyTo(header.AsSpan(4));
        return
        [
            Part.Inline([.. Signature, .. FileType]),
            Part.Wrapped(storeLength),
            Part.Inline(header),
            Part.Of(0, SourceLength),
        ];
    }

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store) => destination.Write(store);

    internal static new JxlEmbedding Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        // Every store box goes, a second one too: beside the new one they would leave a file with no readable store.
        List<(long Offset, long Length)> removed = [];
        Span<byte> description = stackalloc byte[24];
        Span<byte> head = stackalloc byte[2];
        if (ReadAt(stream, start, length, 0, head) == 2 && head[0] == 0xFF && head[1] == 0x0A)
        {
            if (length > uint.MaxValue - 8)
            {
                throw new UnsupportedFormatException("A bare JPEG XL codestream over 4 GB cannot be put in a container here.");
            }

            return new JxlEmbedding(length, bare: true, [], 0);
        }

        // Before the first box that holds the image, after the boxes that must come first.
        long insertAt = -1;
        long position = 0;
        Span<byte> box = stackalloc byte[16];
        while (ReadAt(stream, start, length, position, box[..8]) == 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(box);
            int header = 8;
            if (size == 1)
            {
                if (ReadAt(stream, start, length, position + 8, box[8..]) != 8)
                {
                    break;
                }

                size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(box[8..]), long.MaxValue / 2);
                header = 16;
            }
            else if (size == 0)
            {
                size = length - position;
            }

            if (size < header || size > length - position)
            {
                // What follows the image is kept as it is.
                if (insertAt >= 0)
                {
                    break;
                }

                throw new CorruptDataException("JPEG XL", position, "A box of the file runs past its end.");
            }

            ReadOnlySpan<byte> type = box[4..8];
            if (insertAt < 0 && (type.SequenceEqual("jxlc"u8) || type.SequenceEqual("jxlp"u8)))
            {
                insertAt = position;
            }
            else if (type.SequenceEqual("jumb"u8) && size >= header + description.Length
                && ReadAt(stream, start, length, position + header, description) == description.Length
                && ContentCredentialsLocator.IsStoreDescription(description))
            {
                removed.Add((position, size));
            }

            position += size;
        }

        if (insertAt < 0)
        {
            throw new CorruptDataException("JPEG XL", position, "The container holds no image.");
        }

        if (removed.Count > 0)
        {
            insertAt = Math.Min(insertAt, removed.Min(r => r.Offset));
        }

        return new JxlEmbedding(length, bare: false, removed, insertAt);
    }
}
