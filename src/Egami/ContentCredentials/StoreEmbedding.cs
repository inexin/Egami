using System.Buffers;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>What a piece of the signed file is.</summary>
internal enum PartKind
{
    /// <summary>A range of the file as it was.</summary>
    Source,

    /// <summary>Bytes the signing wrote: a patched field, a new directory.</summary>
    Bytes,

    /// <summary>The manifest store, wrapped as its format wraps it.</summary>
    Store,

    /// <summary>Zeros: what a store that was left in the file is blanked with.</summary>
    Zero,
}

/// <summary>One piece of the signed file, in order. A hard binding leaves out the excluded pieces.</summary>
internal readonly record struct Part(PartKind Kind, long Offset, long Length, byte[]? Bytes, bool Excluded)
{
    internal static Part Of(long offset, long length) => new(PartKind.Source, offset, length, null, false);

    internal static Part Inline(byte[] bytes, bool excluded = false) => new(PartKind.Bytes, 0, bytes.Length, bytes, excluded);

    internal static Part Blank(long length) => new(PartKind.Zero, 0, length, null, false);

    internal static Part Wrapped(long length) => new(PartKind.Store, 0, length, null, true);
}

/// <summary>A field of the source that the signed file holds changed.</summary>
internal readonly record struct Patch(long Offset, byte[] Bytes, bool Excluded = false);

/// <summary>
/// Where a manifest store goes in a file and how it is wrapped there (C2PA Appendix A), worked out before the store exists. A file
/// is laid out as pieces: ranges of the source, bytes the signing wrote and the store. The layout depends on the store's length,
/// which is known once the manifest is laid out, and only what the hard binding leaves out depends on it besides, in formats
/// that keep offsets (an MPF JPEG, a HEIF file), also the bytes of the hash. Offsets count from where the stream stood.
/// </summary>
internal abstract class StoreEmbedding
{
    private const int CopyBuffer = 81_920;

    private protected StoreEmbedding(long sourceLength) => SourceLength = sourceLength;

    /// <summary>Gets the length of the file as it was.</summary>
    internal long SourceLength { get; }

    /// <summary>Gets whether the hash of the rest of the file changes with the store's length.</summary>
    internal virtual bool HashDependsOnStoreLength => false;

    /// <summary>Gets whether the hard binding is a BMFF hash.</summary>
    internal virtual bool IsBmff => false;

    /// <summary>Returns the number of bytes the store takes in the file, wrapped.</summary>
    internal abstract long WrappedLength(int storeLength);

    /// <summary>Returns the file as pieces, for a store of this length.</summary>
    internal abstract IReadOnlyList<Part> Parts(int storeLength);

    /// <summary>Writes the store as the format wraps it.</summary>
    private protected abstract void WriteWrapped(Stream destination, ReadOnlySpan<byte> store);

    /// <summary>Returns the length of the signed file.</summary>
    internal long FinalLength(int storeLength) => Parts(storeLength).Sum(p => p.Length);

    /// <summary>Returns the ranges of the signed file that a data hash leaves out, in order.</summary>
    internal List<(long Start, long Length)> Exclusions(int storeLength)
    {
        List<(long, long)> ranges = [];
        long position = 0;
        foreach (Part part in Parts(storeLength))
        {
            if (part.Excluded && part.Length > 0)
            {
                if (ranges.Count > 0 && ranges[^1].Item1 + ranges[^1].Item2 == position)
                {
                    ranges[^1] = (ranges[^1].Item1, ranges[^1].Item2 + part.Length);
                }
                else
                {
                    ranges.Add((position, part.Length));
                }
            }

            position += part.Length;
        }

        return ranges;
    }

    /// <summary>Returns the SHA-256 hash of the signed file, less what the hard binding leaves out.</summary>
    internal virtual byte[] Hash(Stream source, long start, int storeLength)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBuffer);
        try
        {
            foreach (Part part in Parts(storeLength))
            {
                if (!part.Excluded)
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

    /// <summary>Writes the file with the store in its place.</summary>
    internal void Write(Stream source, long start, Stream destination, ReadOnlyMemory<byte> store)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBuffer);
        try
        {
            foreach (Part part in Parts(store.Length))
            {
                if (part.Kind == PartKind.Store)
                {
                    WriteWrapped(destination, store.Span);
                }
                else
                {
                    Feed(part, source, start, buffer, destination.Write);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Feeds the bytes of a piece to a sink.</summary>
    private protected static void Feed(Part part, Stream source, long start, byte[] buffer, Action<ReadOnlySpan<byte>> sink)
    {
        switch (part.Kind)
        {
            case PartKind.Bytes:
                sink(part.Bytes);
                break;
            case PartKind.Zero:
                Array.Clear(buffer);
                for (long left = part.Length; left > 0; left -= buffer.Length)
                {
                    sink(buffer.AsSpan(0, (int)Math.Min(buffer.Length, left)));
                }

                break;
            case PartKind.Source:
                source.Position = start + part.Offset;
                for (long left = part.Length; left > 0;)
                {
                    int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                    if (read <= 0)
                    {
                        throw new EndOfStreamException("The file ended while it was being signed.");
                    }

                    sink(buffer.AsSpan(0, read));
                    left -= read;
                }

                break;
            default:
                throw new InvalidOperationException("A piece of the file is not a source range or bytes.");
        }
    }

    /// <summary>Returns the layout for a file, or <see langword="null"/> when its format is not one a store is embedded in here.</summary>
    /// <param name="stream">The file, seekable.</param>
    /// <param name="start">Where the file starts in the stream.</param>
    /// <param name="length">The length of the file.</param>
    /// <param name="old">What the file holds as its store, or <see langword="null"/>.</param>
    internal static StoreEmbedding? Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        Span<byte> head = stackalloc byte[12];
        int read = ReadAt(stream, start, length, 0, head);
        if (read >= 2 && head[0] == 0xFF && head[1] == 0xD8)
        {
            return JpegEmbedding.Plan(stream, start, length, old);
        }

        if (read >= 8 && head[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]))
        {
            return PngEmbedding.Plan(stream, start, length, old);
        }

        if (read >= 8 && ((head[0] == 'I' && head[1] == 'I' && head[2] is 42 or 43 && head[3] == 0)
            || (head[0] == 'M' && head[1] == 'M' && head[2] == 0 && head[3] is 42 or 43)))
        {
            return TiffEmbedding.Plan(stream, start, length, old);
        }

        if (read >= 6 && (head[..6].SequenceEqual("GIF87a"u8) || head[..6].SequenceEqual("GIF89a"u8)))
        {
            return GifEmbedding.Plan(stream, start, length, old);
        }

        if (read >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8))
        {
            return WebpEmbedding.Plan(stream, start, length, old);
        }

        if (read >= 2 && head[0] == 0xFF && head[1] == 0x0A)
        {
            return JxlEmbedding.Plan(stream, start, length, old);
        }

        if (read >= 12 && head[..12].SequenceEqual((ReadOnlySpan<byte>)[0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A]))
        {
            return JxlEmbedding.Plan(stream, start, length, old);
        }

        return read >= 12 && head[4..8].SequenceEqual("ftyp"u8) ? BmffEmbedding.Plan(stream, start, length, old) : null;
    }

    private protected static int ReadAt(Stream stream, long start, long length, long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= length)
        {
            return 0;
        }

        stream.Position = start + offset;
        Span<byte> target = buffer[..(int)Math.Min(buffer.Length, length - offset)];
        return stream.ReadAtLeast(target, target.Length, throwOnEndOfStream: false);
    }

    private protected static byte[] ReadBytes(Stream stream, long start, long length, long offset, int count)
    {
        byte[] bytes = new byte[count];
        if (ReadAt(stream, start, length, offset, bytes) != count)
        {
            throw new CorruptDataException("C2PA", offset, "The file ends where more was expected.");
        }

        return bytes;
    }

    /// <summary>Returns the ranges of a file left once the removed ones are taken out, in order.</summary>
    private protected static List<(long Offset, long Length)> Kept(long length, IEnumerable<(long Offset, long Length)> removed)
    {
        List<(long, long)> kept = [];
        long at = 0;
        foreach ((long offset, long size) in removed.OrderBy(r => r.Offset))
        {
            if (offset > at)
            {
                kept.Add((at, offset - at));
            }

            at = Math.Max(at, offset + size);
        }

        if (length > at)
        {
            kept.Add((at, length - at));
        }

        return kept;
    }

    /// <summary>
    /// Adds the kept ranges of the file that lie before <paramref name="insertAt"/> and then, after the pieces <paramref name="insert"/>
    /// adds, the rest. A range that holds a patched field is cut around the patch.
    /// </summary>
    private protected static List<Part> Splice(
        IReadOnlyList<(long Offset, long Length)> kept, long insertAt, Action<List<Part>> insert, IReadOnlyList<Patch>? patches = null)
    {
        List<Part> parts = [];
        bool inserted = false;
        foreach ((long offset, long length) in kept)
        {
            long end = offset + length;
            if (!inserted && insertAt >= offset && insertAt <= end)
            {
                AddRange(parts, offset, insertAt - offset, patches);
                insert(parts);
                inserted = true;
                AddRange(parts, insertAt, end - insertAt, patches);
                continue;
            }

            if (!inserted && insertAt < offset)
            {
                insert(parts);
                inserted = true;
            }

            AddRange(parts, offset, length, patches);
        }

        if (!inserted)
        {
            insert(parts);
        }

        return parts;
    }

    /// <summary>Adds a range of the source as pieces, with the patched fields in it changed.</summary>
    private protected static void AddRange(List<Part> parts, long offset, long length, IReadOnlyList<Patch>? patches)
    {
        long end = offset + length;
        long at = offset;
        if (patches is not null)
        {
            // The patches are in order: start at the first one in the range.
            int low = 0, high = patches.Count;
            while (low < high)
            {
                int middle = (low + high) >>> 1;
                if (patches[middle].Offset < offset)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            for (int i = low; i < patches.Count && patches[i].Offset < end; i++)
            {
                Patch patch = patches[i];
                if (patch.Offset < at)
                {
                    continue;
                }

                if (patch.Offset > at)
                {
                    parts.Add(Part.Of(at, patch.Offset - at));
                }

                parts.Add(Part.Inline(patch.Bytes, patch.Excluded));
                at = patch.Offset + patch.Bytes.Length;
            }
        }

        if (end > at)
        {
            parts.Add(Part.Of(at, end - at));
        }
    }

    /// <summary>Maps positions of the source to positions of the signed file, around what was taken out and put in.</summary>
    private protected sealed class Remap
    {
        private readonly (long Offset, long Length)[] _removed;
        private readonly long[] _before;   // the length of the removed ranges before each one, and of all of them
        private readonly long _insertAt;
        private readonly long _inserted;

        internal Remap(IReadOnlyList<(long Offset, long Length)> removed, long insertAt, long inserted)
        {
            _removed = [.. removed.OrderBy(r => r.Offset)];
            _before = new long[_removed.Length + 1];
            for (int i = 0; i < _removed.Length; i++)
            {
                _before[i + 1] = _before[i] + _removed[i].Length;
            }

            (_insertAt, _inserted) = (insertAt, inserted);
        }

        /// <summary>Returns where a position of the source is in the signed file.</summary>
        internal long this[long position]
        {
            get
            {
                // The ranges that begin before the position; the last may hold it.
                int low = 0, high = _removed.Length;
                while (low < high)
                {
                    int middle = (low + high) >>> 1;
                    if (_removed[middle].Offset < position)
                    {
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle;
                    }
                }

                long mapped = position - _before[low];
                if (low > 0 && _removed[low - 1].Offset + _removed[low - 1].Length > position)
                {
                    mapped += _removed[low - 1].Offset + _removed[low - 1].Length - position;
                }

                return position >= _insertAt ? mapped + _inserted : mapped;
            }
        }
    }
}
