namespace Egami.ContentCredentials;

/// <summary>A manifest store in a GIF file (C2PA A.3.10): an application extension "C2PA_GIF" before the first image, the store in its data sub-blocks.</summary>
internal sealed class GifEmbedding : StoreEmbedding
{
    private const int Header = 14; // introducer, label, block size, "C2PA_GIF", and the authentication code 1.0.0

    private readonly List<(long Offset, long Length)> _kept;
    private readonly long _insertAt;

    private GifEmbedding(long length, List<(long Offset, long Length)> removed, long insertAt)
        : base(length)
    {
        _kept = Kept(length, removed);
        _insertAt = insertAt;
    }

    internal override long WrappedLength(int storeLength) => Header + storeLength + ((storeLength + 254) / 255) + 1;

    internal override IReadOnlyList<Part> Parts(int storeLength) =>
        Splice(_kept, _insertAt, parts => parts.Add(Part.Wrapped(WrappedLength(storeLength))));

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store)
    {
        destination.Write([0x21, 0xFF, 0x0B, (byte)'C', (byte)'2', (byte)'P', (byte)'A', (byte)'_', (byte)'G', (byte)'I', (byte)'F', 0x01, 0x00, 0x00]);
        for (int at = 0; at < store.Length; at += 255)
        {
            ReadOnlySpan<byte> block = store.Slice(at, Math.Min(255, store.Length - at));
            destination.WriteByte((byte)block.Length);
            destination.Write(block);
        }

        destination.WriteByte(0);
    }

    internal static new GifEmbedding Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        List<(long Offset, long Length)> removed = old is { Ranges.Count: > 0 } found ? [.. found.Ranges] : [];
        Span<byte> head = stackalloc byte[13];
        if (ReadAt(stream, start, length, 0, head) != 13)
        {
            throw new CorruptDataException("GIF", 0, "The GIF ends inside its header.");
        }

        // After the screen descriptor and the global color table, before anything else: the first image comes after it.
        long insertAt = 13 + ((head[10] & 0x80) != 0 ? 3L << ((head[10] & 7) + 1) : 0);
        if (insertAt > length)
        {
            throw new CorruptDataException("GIF", 13, "The GIF ends inside its color table.");
        }

        if (removed.Count > 0)
        {
            insertAt = Math.Min(insertAt, removed.Min(r => r.Offset));
        }

        return new GifEmbedding(length, removed, insertAt);
    }
}
