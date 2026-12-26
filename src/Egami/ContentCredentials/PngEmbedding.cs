using System.Buffers.Binary;

using Egami.Formats;

namespace Egami.ContentCredentials;

/// <summary>A manifest store in a PNG file (C2PA A.3.2): a <c>caBX</c> chunk before the first <c>IDAT</c>, left out whole with its CRC (16.3.1.4).</summary>
internal sealed class PngEmbedding : StoreEmbedding
{
    private const uint CredentialsChunk = 0x63614258; // caBX

    private readonly List<(long Offset, long Length)> _kept;
    private readonly long _insertAt;

    private PngEmbedding(long length, List<(long Offset, long Length)> removed, long insertAt)
        : base(length)
    {
        _kept = Kept(length, removed);
        _insertAt = insertAt;
    }

    internal override long WrappedLength(int storeLength) => storeLength + 12L; // length, type, data and CRC of the chunk

    internal override IReadOnlyList<Part> Parts(int storeLength) =>
        Splice(_kept, _insertAt, parts => parts.Add(Part.Wrapped(WrappedLength(storeLength))));

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store)
    {
        Span<byte> head = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(head, (uint)store.Length);
        BinaryPrimitives.WriteUInt32BigEndian(head[4..], CredentialsChunk);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.Update(Crc32.Update(0, head[4..]), store));
        destination.Write(head);
        destination.Write(store);
        destination.Write(crc);
    }

    internal static new PngEmbedding Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        // Every caBX chunk goes, the ones a reader refuses too (a second, or one after the image data): beside the new one they
        // would leave a file with no readable store.
        List<(long Offset, long Length)> removed = [];
        long insertAt = -1;
        Span<byte> head = stackalloc byte[8];
        long position = 8;
        while (ReadAt(stream, start, length, position, head) == 8)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(head);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
            if (type == 0x49444154)
            {
                insertAt = insertAt < 0 ? position : insertAt;
            }
            else if (type == CredentialsChunk)
            {
                if (12L + size > length - position)
                {
                    throw new CorruptDataException("PNG", position, "A caBX chunk runs past the end of the file.");
                }

                removed.Add((position, 12L + size));
            }

            if (type == 0x49454E44)
            {
                break;
            }

            position += 12L + size;
        }

        if (insertAt < 0)
        {
            throw new CorruptDataException("PNG", position, "The PNG has no image data to put Content Credentials before.");
        }

        if (removed.Count > 0 && removed[0].Offset < insertAt)
        {
            insertAt = removed[0].Offset;
        }

        return new PngEmbedding(length, removed, insertAt);
    }
}
