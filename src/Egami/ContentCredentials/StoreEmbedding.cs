using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

using Egami.Formats;

namespace Egami.ContentCredentials;

/// <summary>
/// Where a manifest store goes in a JPEG or PNG file and how it is wrapped there (C2PA Appendix A.3.1 and A.3.2), worked out
/// before the store exists: what is kept of the file, where the store goes among it, and how big the part of the file is that
/// the hard binding leaves out once the store's length is known. Offsets count from where the stream stood.
/// </summary>
internal sealed class StoreEmbedding
{
    private const int JpegSegmentData = 65_517; // 65,535 less the length field, "JP", the instance and sequence, and the box header
    private const int JpegSegmentOverhead = 4 + 2 + 2 + 4 + 8; // marker, length, "JP", instance, sequence, LBox and TBox

    private readonly bool _jpeg;
    private readonly ushort _instance;

    private StoreEmbedding(
        bool jpeg, long length, List<(long Offset, long Length)> before, List<(long Offset, long Length)> after, ushort instance)
    {
        _jpeg = jpeg;
        SourceLength = length;
        Before = before;
        After = after;
        _instance = instance;
        BeforeLength = before.Sum(r => r.Length);
    }

    /// <summary>Gets the length of the file.</summary>
    internal long SourceLength { get; }

    /// <summary>Gets the ranges of the file that come before the store, the old store's place left out.</summary>
    internal List<(long Offset, long Length)> Before { get; }

    /// <summary>Gets the ranges of the file that come after the store, the old store's place left out.</summary>
    internal List<(long Offset, long Length)> After { get; }

    /// <summary>Gets how many bytes of the new file come before the store: where the hard binding's exclusion starts.</summary>
    internal long BeforeLength { get; }

    /// <summary>Returns the layout for a file, or <see langword="null"/> when its format is not one a store is embedded in here.</summary>
    /// <param name="stream">The file, seekable.</param>
    /// <param name="start">Where the file starts in the stream.</param>
    /// <param name="length">The length of the file.</param>
    /// <param name="old">What the file holds as its store, or <see langword="null"/>.</param>
    internal static StoreEmbedding? Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        Span<byte> head = stackalloc byte[8];
        int read = ReadAt(stream, start, length, 0, head);
        if (read >= 2 && head[0] == 0xFF && head[1] == 0xD8)
        {
            return PlanJpeg(stream, start, length, old);
        }

        return read == 8 && head.SequenceEqual((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10])
            ? PlanPng(stream, start, length, old)
            : null;
    }

    /// <summary>Returns the length of what the hard binding leaves out of the file: the store and what its format wraps around it.</summary>
    internal long ExclusionLength(int storeLength)
    {
        if (!_jpeg)
        {
            return storeLength + 12L; // length, type, data and CRC of the chunk
        }

        int segments = Segments(storeLength);
        return (long)segments * JpegSegmentOverhead + (storeLength - 8);
    }

    /// <summary>Feeds the bytes of the file that the hard binding covers to a hash: the file without the store.</summary>
    internal void Hash(Stream stream, long start, IncrementalHash hash)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            foreach ((long offset, long length) in Before.Concat(After))
            {
                Copy(stream, start + offset, length, buffer, hash.AppendData);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Writes the file with the store in its place.</summary>
    internal void Write(Stream source, long start, Stream destination, ReadOnlyMemory<byte> store)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            foreach ((long offset, long length) in Before)
            {
                Copy(source, start + offset, length, buffer, destination.Write);
            }

            WriteStore(destination, store.Span);
            foreach ((long offset, long length) in After)
            {
                Copy(source, start + offset, length, buffer, destination.Write);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void Copy(Stream source, long position, long length, byte[] buffer, Action<ReadOnlySpan<byte>> sink)
    {
        source.Position = position;
        while (length > 0)
        {
            int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
            if (read <= 0)
            {
                throw new EndOfStreamException("The file ended while it was being signed.");
            }

            sink(buffer.AsSpan(0, read));
            length -= read;
        }
    }

    private void WriteStore(Stream destination, ReadOnlySpan<byte> store)
    {
        if (!_jpeg)
        {
            Span<byte> head = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(head, (uint)store.Length);
            BinaryPrimitives.WriteUInt32BigEndian(head[4..], PngCredentialsChunk);
            Span<byte> crc = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.Update(Crc32.Update(0, head[4..]), store));
            destination.Write(head);
            destination.Write(store);
            destination.Write(crc);
            return;
        }

        // A.3.1: APP11 segments in order and contiguous; each repeats the box's length and type (ISO 19566-5, D.2).
        ReadOnlySpan<byte> payload = store[8..];
        int segments = Segments(store.Length);
        Span<byte> segment = stackalloc byte[JpegSegmentOverhead];
        for (int i = 0; i < segments; i++)
        {
            ReadOnlySpan<byte> part = payload.Slice(i * JpegSegmentData, Math.Min(JpegSegmentData, payload.Length - (i * JpegSegmentData)));
            segment[0] = 0xFF;
            segment[1] = 0xEB;
            BinaryPrimitives.WriteUInt16BigEndian(segment[2..], (ushort)(JpegSegmentOverhead - 2 + part.Length));
            segment[4] = (byte)'J';
            segment[5] = (byte)'P';
            BinaryPrimitives.WriteUInt16BigEndian(segment[6..], _instance);
            BinaryPrimitives.WriteUInt32BigEndian(segment[8..], (uint)(i + 1));
            store[..8].CopyTo(segment[12..]);
            destination.Write(segment);
            destination.Write(part);
        }
    }

    private static int Segments(int storeLength) => Math.Max(1, (storeLength - 8 + JpegSegmentData - 1) / JpegSegmentData);

    private const uint PngCredentialsChunk = 0x63614258; // caBX

    private static int ReadAt(Stream stream, long start, long length, long offset, Span<byte> buffer)
    {
        if (offset >= length)
        {
            return 0;
        }

        stream.Position = start + offset;
        Span<byte> target = buffer[..(int)Math.Min(buffer.Length, length - offset)];
        return stream.ReadAtLeast(target, target.Length, throwOnEndOfStream: false);
    }

    // The kept ranges of a file around the old store's place, which holds nothing of the file.
    private static (List<(long, long)> Before, List<(long, long)> After) Split(
        long length, long insertAt, IReadOnlyList<(long Offset, long Length)> removed)
    {
        List<(long, long)> before = [];
        List<(long, long)> after = [];
        long at = 0;
        foreach ((long offset, long size) in removed.OrderBy(r => r.Offset))
        {
            Add(before, after, at, offset, insertAt);
            at = offset + size;
        }

        Add(before, after, at, length, insertAt);
        return (before, after);
    }

    private static void Add(List<(long, long)> before, List<(long, long)> after, long from, long to, long insertAt)
    {
        if (from < insertAt)
        {
            long end = Math.Min(to, insertAt);
            if (end > from)
            {
                before.Add((from, end - from));
            }
        }

        long begin = Math.Max(from, insertAt);
        if (to > begin)
        {
            after.Add((begin, to - begin));
        }
    }

    private static StoreEmbedding PlanPng(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        // A.3.2: before the first IDAT; a store the file has is replaced where it stands.
        List<(long Offset, long Length)> removed = old is { Ranges.Count: > 0 } found ? [.. found.Ranges] : [];
        long insertAt = -1;
        Span<byte> head = stackalloc byte[8];
        long position = 8;
        while (ReadAt(stream, start, length, position, head) == 8)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(head);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
            if (type == 0x49444154)
            {
                insertAt = position;
                break;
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

        if (removed.Count > 0)
        {
            insertAt = removed[0].Offset;
        }

        (List<(long, long)> before, List<(long, long)> after) = Split(length, insertAt, removed);
        return new StoreEmbedding(false, length, before, after, 0);
    }

    private static StoreEmbedding PlanJpeg(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        List<(long Offset, long Length)> removed = old is { Ranges.Count: > 0 } found ? [.. found.Ranges] : [];
        HashSet<ushort> instances = [];
        int stores = 0;
        long position = 2;
        long leading = 2;
        bool inLeadingRun = true;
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

            if (code == 0xEB && ReadAt(stream, start, length, position + 4, head[..8]) == 8 && head[0] == (byte)'J' && head[1] == (byte)'P')
            {
                instances.Add(BinaryPrimitives.ReadUInt16BigEndian(head[2..]));
                if (BinaryPrimitives.ReadUInt32BigEndian(head[4..]) == 1 && IsStoreSegment(stream, start, length, position))
                {
                    stores++;
                }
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

        ushort instance = 1;
        while (instances.Contains(instance))
        {
            instance++;
        }

        long insertAt = removed.Count > 0 ? removed.Min(r => r.Offset) : leading;
        (List<(long, long)> before, List<(long, long)> after) = Split(length, insertAt, removed);
        return new StoreEmbedding(true, length, before, after, instance);
    }

    // The first APP11 segment of a box that is a C2PA store: marker, length, "JP", instance, sequence, box header, then jumd.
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
}
