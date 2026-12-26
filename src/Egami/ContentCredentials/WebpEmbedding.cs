using System.Buffers.Binary;

namespace Egami.ContentCredentials;

/// <summary>
/// A manifest store in a WebP file (C2PA A.3.9): a <c>C2PA</c> chunk, the last of the RIFF. The RIFF's size field changes with the
/// store, so the hard binding leaves it out (16.3.1.6).
/// </summary>
internal sealed class WebpEmbedding : StoreEmbedding
{
    private readonly List<(long Offset, long Length)> _kept;
    private readonly long _riffEnd;
    private readonly long _removedLength;
    private readonly int _pad;   // 1 where the last chunk kept lacks its pad byte, which goes before the store

    private WebpEmbedding(long length, List<(long Offset, long Length)> removed, long riffEnd, int pad)
        : base(length)
    {
        _pad = pad;
        _kept = Kept(length, removed);
        _riffEnd = riffEnd;
        _removedLength = removed.Sum(r => r.Length);
    }

    internal override long WrappedLength(int storeLength) => 8L + storeLength + (storeLength & 1);

    internal override IReadOnlyList<Part> Parts(int storeLength)
    {
        long riffSize = _riffEnd - _removedLength + _pad + WrappedLength(storeLength) - 8;
        if (riffSize > uint.MaxValue)
        {
            throw new UnsupportedFormatException("A WebP file is limited to 4 GB.");
        }

        byte[] size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)riffSize);

        // The chunk goes at the end of the RIFF; whatever follows the RIFF stays after it.
        return Splice(
            _kept,
            _riffEnd,
            parts =>
            {
                if (_pad != 0)
                {
                    parts.Add(Part.Inline([0]));
                }

                parts.Add(Part.Wrapped(WrappedLength(storeLength)));
            },
            [new Patch(4, size, Excluded: true)]);
    }

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store)
    {
        Span<byte> head = stackalloc byte[8];
        "C2PA"u8.CopyTo(head);
        BinaryPrimitives.WriteUInt32LittleEndian(head[4..], (uint)store.Length);
        destination.Write(head);
        destination.Write(store);
        if ((store.Length & 1) != 0)
        {
            destination.WriteByte(0);
        }
    }

    internal static new WebpEmbedding Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        // Every C2PA chunk goes: beside the new one, a second would leave a file with no readable store.
        List<(long Offset, long Length)> removed = [];
        int pad = 0;
        Span<byte> head = stackalloc byte[8];
        if (ReadAt(stream, start, length, 0, head) != 8)
        {
            throw new CorruptDataException("WebP", 0, "The file ends inside its header.");
        }

        long end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        if (end > length || end < 12)
        {
            throw new CorruptDataException("WebP", 4, "The RIFF size does not fit the file.");
        }

        // The chunk goes where the RIFF ends, so the chunks before it must end exactly there: otherwise it would land inside
        // another chunk's data and no reader would find it.
        long position = 12;
        while (position < end)
        {
            if (position + 8 > end || ReadAt(stream, start, length, position, head) != 8)
            {
                throw new CorruptDataException("WebP", position, "The chunks do not end where the RIFF does.");
            }

            long chunkEnd = position + 8 + BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (chunkEnd > end)
            {
                throw new CorruptDataException("WebP", position, "A chunk runs past the end of the RIFF.");
            }

            long next = chunkEnd + (chunkEnd & 1) > end ? end : chunkEnd + (chunkEnd & 1);
            if (head[..4].SequenceEqual("C2PA"u8))
            {
                removed.Add((position, next - position));
            }
            else
            {
                pad = chunkEnd + (chunkEnd & 1) > end ? 1 : 0;
            }

            position = next;
        }

        return new WebpEmbedding(length, removed, end, pad);
    }
}
